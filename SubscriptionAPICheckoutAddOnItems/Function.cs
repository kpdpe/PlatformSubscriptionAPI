using Amazon.Lambda.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScanPay.DataModel.Model;
using ScanPay.Payment.Model;
using ScanPay.Subscription.Model;
using ScanPay.SubscriptionService;
using ScanPay.Utility.Model;
using ScanPay.Wallet.Model;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using static ScanPay.Utility.Model.ResponseStatusException;

// Assembly attribute to enable the Lambda function's JSON input to be converted into a .NET class.
[assembly: LambdaSerializer(typeof(Amazon.Lambda.Serialization.Json.JsonSerializer))]

namespace ScanPay.Lambda.CheckoutAddOnItems
{
    public class Function : BaseLambdaClient
    {
        private const string OperationName = "CheckoutAddOnItems::FunctionHandler";

        public async Task<object> FunctionHandler(JObject request, ILambdaContext context)
        {
            return await ProxyExecApiAsync<CheckoutAddOnItemsRequest, object>(
                context: context,
                operation: OperationName,
                request: request,
                action: async normalizedRequest =>
                {
                    string accountID = FormatValue.NotEmptyValue(normalizedRequest.OwnerAccountID) ? normalizedRequest.OwnerAccountID : normalizedRequest.AccountID;
                    if (FormatValue.EmptyValue(accountID))
                    {
                        throw ResponseStatusFactory.BadRequest("Invalid account id");
                    }

                    // check default payment source
                    WalletPaymentSource defaultPaymentSource = await WalletOperation.GetDefaultPaymentSourceAsync(accountID, context);
                    if (FormatValue.IsNull(defaultPaymentSource) || FormatValue.EmptyValue(defaultPaymentSource.PaymentMethodID))
                    {
                        throw ResponseStatusFactory.NotFound("No default payment source found");
                    }

                    return await SubscriptionManager.CheckoutAddOnItemsAsync(accountID, context);
                },
                correlationID: GetCorrelationID(request, context),
                serviceName: "SubscriptionAPI",
                dataFactory: () => new Dictionary<string, string>
                {
                    ["component"] = "CheckoutAddOnItems",
                    ["lambda_request_id"] = context?.AwsRequestId ?? "",
                    ["operation"] = OperationName,
                });
        }
        public async Task<CheckoutAddOnItemsResponse> FunctionHandler(CheckoutAddOnItemsRequest request, ILambdaContext context)
        {
            return await ExecApiAsync(
                context: context,
                correlationID: request?.CorrelationID ?? FormatValue.NewID(),
                request: request,
                operation: OperationName,
                action: async () =>
                {
                    string accountID = FormatValue.NotEmptyValue(request.OwnerAccountID) ? request.OwnerAccountID : request.AccountID;
                    if (FormatValue.EmptyValue(accountID))
                    {
                        throw new Exception("Invalid account id");
                    }

                    // check default payment source
                    WalletPaymentSource defaultPaymentSource = await WalletOperation.GetDefaultPaymentSourceAsync(accountID, context);
                    if (FormatValue.IsNull(defaultPaymentSource) || FormatValue.EmptyValue(defaultPaymentSource.PaymentMethodID))
                    {
                        throw new Exception("No default payment source found");
                    }

                    return await SubscriptionManager.CheckoutAddOnItemsAsync(accountID, context);
                },
                accountID: request?.AccountID ?? "",
                serviceName: "SubscriptionAPI",
                dataFactory: () => new Dictionary<string, string>
                {
                    ["component"] = "CheckoutAddOnItems",
                    ["lambda_request_id"] = context?.AwsRequestId ?? "",
                    ["operation"] = OperationName,
                    ["account_id"] = request?.AccountID ?? "",
                });

        }
    }
}
